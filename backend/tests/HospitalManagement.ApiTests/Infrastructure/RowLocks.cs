using Npgsql;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// Holds a row lock from a test connection, so requests that need the row queue up behind it in a known order
/// (Q-085, as F-02.8 holds an uncommitted row).
/// </summary>
public sealed class RowLockHolder : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private RowLockHolder(NpgsqlConnection c, NpgsqlTransaction t) { _connection = c; _transaction = t; }
    public int ProcessId => _connection.ProcessID;

    public static Task<RowLockHolder> LockPatientAsync(string connectionString, int patientId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Patients" WHERE "Id" = @id FOR UPDATE""", patientId);

    /// <summary>A doctor's row: an emergency access locks its holder's profile before it counts (R-155).</summary>
    public static Task<RowLockHolder> LockDoctorAsync(string connectionString, int doctorId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Doctors" WHERE "Id" = @id FOR UPDATE""", doctorId);

    /// <summary>Holds a lock on a nurse row, as a grant of emergency access by that nurse takes it (R-155).</summary>
    public static Task<RowLockHolder> LockNurseAsync(string connectionString, int nurseId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Nurses" WHERE "Id" = @id FOR UPDATE""", nurseId);

    /// <summary>Holds a lock on an emergency access row, as ending it takes it (Q-173).</summary>
    public static Task<RowLockHolder> LockEmergencyAccessAsync(string connectionString, int grantId) =>
        LockAsync(connectionString, """SELECT 1 FROM "EmergencyAccessGrants" WHERE "Id" = @id FOR UPDATE""", grantId);

    /// <summary>
    /// As <see cref="LockPatientAsync"/>, but an insert that only references the patient does not wait: what waits is a
    /// request that locks or changes the row itself (R-160).
    /// </summary>
    public static Task<RowLockHolder> LockPatientExceptKeyAsync(string connectionString, int patientId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Patients" WHERE "Id" = @id FOR NO KEY UPDATE""", patientId);

    /// <summary>Holds a lock on an appointment, as its update, cancellation and status correction take it (R-088).</summary>
    public static Task<RowLockHolder> LockAppointmentAsync(string connectionString, int appointmentId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Appointments" WHERE "Id" = @id FOR UPDATE""", appointmentId);

    /// <summary>Holds a lock on a medical record, as its signature, deletion and addenda take it (R-100, R-105).</summary>
    public static Task<RowLockHolder> LockMedicalRecordAsync(string connectionString, int recordId) =>
        LockAsync(connectionString, """SELECT 1 FROM "MedicalRecords" WHERE "Id" = @id FOR UPDATE""", recordId);

    /// <summary>Holds a lock on a stay, as its discharge, cancellation and reopening take it (R-160).</summary>
    public static Task<RowLockHolder> LockAdmissionAsync(string connectionString, int admissionId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Admissions" WHERE "Id" = @id FOR UPDATE""", admissionId);

    /// <summary>As <see cref="LockAdmissionAsync"/>, but an insert that only references the stay does not wait (R-161).</summary>
    public static Task<RowLockHolder> LockAdmissionExceptKeyAsync(string connectionString, int admissionId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Admissions" WHERE "Id" = @id FOR NO KEY UPDATE""", admissionId);

    /// <summary>Holds a lock on a department, as an admission to it and its deletion take it (R-160).</summary>
    public static Task<RowLockHolder> LockDepartmentAsync(string connectionString, int departmentId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Departments" WHERE "Id" = @id FOR UPDATE""", departmentId);

    /// <summary>A user's row, which every first request of a sign-in needs (R-164).</summary>
    public static Task<RowLockHolder> LockUserAsync(string connectionString, int userId) =>
        LockAsync(connectionString, """SELECT 1 FROM "Users" WHERE "Id" = @id FOR UPDATE""", userId);

    /// <summary>A deactivation that is not saved yet: committed on release, undone on rollback (R-007).</summary>
    public static Task<RowLockHolder> DeactivateUserUncommittedAsync(string connectionString, int userId) =>
        LockAsync(connectionString, """UPDATE "Users" SET "IsActive" = false WHERE "Id" = @id RETURNING 1""", userId);

    /// <summary>A nurse profile linked to an account, not saved yet: committed on release (R-128).</summary>
    public static Task<RowLockHolder> LinkNurseUncommittedAsync(string connectionString, int nurseId, int userId) =>
        UpdateUncommittedAsync(connectionString, """UPDATE "Nurses" SET "UserId" = @value WHERE "Id" = @id""", nurseId, userId);

    /// <summary>As <see cref="LinkNurseUncommittedAsync"/>, for a doctor profile (R-134).</summary>
    public static Task<RowLockHolder> LinkDoctorUncommittedAsync(string connectionString, int doctorId, int userId) =>
        UpdateUncommittedAsync(connectionString, """UPDATE "Doctors" SET "UserId" = @value WHERE "Id" = @id""", doctorId, userId);

    /// <summary>A nurse profile with another email, not saved yet: committed on release (R-128).</summary>
    public static Task<RowLockHolder> ChangeNurseEmailUncommittedAsync(string connectionString, int nurseId, string email) =>
        UpdateUncommittedAsync(connectionString, """UPDATE "Nurses" SET "Email" = @value WHERE "Id" = @id""", nurseId, email);

    /// <summary>As <see cref="ChangeNurseEmailUncommittedAsync"/>, for a doctor profile (R-134).</summary>
    public static Task<RowLockHolder> ChangeDoctorEmailUncommittedAsync(string connectionString, int doctorId, string email) =>
        UpdateUncommittedAsync(connectionString, """UPDATE "Doctors" SET "Email" = @value WHERE "Id" = @id""", doctorId, email);

    private static async Task<RowLockHolder> UpdateUncommittedAsync(string connectionString, string sql, int id, object value)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var update = new NpgsqlCommand(sql, connection, transaction);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("value", value);
        Assert.Equal(1, await update.ExecuteNonQueryAsync()); // rule 18
        return new RowLockHolder(connection, transaction);
    }

    /// <summary>An uncommitted profile: inserts of the same Keycloak id wait until it is rolled back.</summary>
    public static async Task<RowLockHolder> InsertUserUncommittedAsync(string connectionString, string keycloakId)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO "Users" ("KeycloakId", "UserName", "IsActive", "CreatedAt", "PatientAutoLinkBlocked", "NurseAutoLinkBlocked", "DoctorAutoLinkBlocked")
            VALUES (@subject, 'uncommitted', true, now(), false, false, false)
            """, connection, transaction);
        insert.Parameters.AddWithValue("subject", keycloakId);
        Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        return new RowLockHolder(connection, transaction);
    }

    private static async Task<RowLockHolder> LockAsync(string connectionString, string sql, int id)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        // Assertion rule 18: the row must exist, or nothing is locked and a race test proves nothing.
        Assert.Equal(1, Convert.ToInt32(await command.ExecuteScalarAsync() ?? 0, System.Globalization.CultureInfo.InvariantCulture));
        return new RowLockHolder(connection, transaction);
    }

    public Task ReleaseAsync() => _transaction.CommitAsync();

    public Task RollbackAsync() => _transaction.RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

public static class RowLocks
{
    /// <summary>
    /// Waits until at least <paramref name="count"/> backends wait on the holder, directly or queued behind another waiter
    /// (a second waiter on a row is blocked by the first, not by the holder). The API tests run one at a time
    /// (one collection), so every waiter is this test's request. Fails with what it saw (rule 9).
    /// </summary>
    public static async Task WaitUntilWaitingAsync(string connectionString, int holderPid, int count, TimeSpan timeout, string what)
    {
        await using var probe = new NpgsqlConnection(connectionString);
        await probe.OpenAsync();
        var stopAt = DateTime.UtcNow + timeout;
        var waiting = 0;
        while (waiting < count && DateTime.UtcNow < stopAt)
        {
            await using var query = new NpgsqlCommand("""
                WITH RECURSIVE chain(pid) AS (
                    SELECT pid FROM pg_stat_activity WHERE @holder = ANY(pg_blocking_pids(pid))
                    UNION
                    SELECT a.pid FROM pg_stat_activity a JOIN chain c ON c.pid = ANY(pg_blocking_pids(a.pid)))
                SELECT count(*)::int FROM chain
                """, probe);
            query.Parameters.AddWithValue("holder", holderPid);
            waiting = (int)(await query.ExecuteScalarAsync())!;
            if (waiting < count) await Task.Delay(50); // poll interval of a condition wait with a deadline
        }
        // Assertion rule 16 exception: a wait condition, not the result; the outcome is asserted exactly by the test.
        Assert.True(waiting >= count, $"Waited {timeout.TotalSeconds:0} s for {what}; {waiting} of {count} requests waited on the locked row");
    }
}
