using Data;
using HospitalManagement.ApiTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HospitalManagement.ApiTests.Reliability;

/// <summary>
/// R-122 and R-142: the migration of phase C (RISK_REGISTER Q-158, Q-162) stops, with the visit's id and before any
/// change, when a visit already has two live drafts, so nobody's clinical text is hidden or changed without a decision.
/// A deleted draft or a signed record does not count. Existing versions keep their doctor as their only editor. Each test
/// has its own database in the shared PostgreSQL container, migrated to the migration before this one.
/// </summary>
[Collection(ApiCollection.Name)]
[Trait("Category", "Reliability")]
public class NurseDraftMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261215120000_DoctorEmailAndAutoLink";
    private const string ThisMigration = "20261216120000_NurseDraftAndVitals";

    private readonly ApiFixture _fixture;
    private readonly List<string> _databases = new();

    public NurseDraftMigrationTests(ApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        foreach (var name in _databases)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    [Trait("Risk", "R-122")]
    [Trait("Scenario", "F-19.2")]
    public async Task Migration_TwoLiveDraftsOfOneVisit_StopsWithTheVisitsId_AndChangesNothing()
    {
        var (cs, db) = await PreviousDatabaseAsync();
        await using var owned = db;
        await using var connection = await OpenAsync(cs);
        var (patient, doctor) = await PatientAndDoctorAsync(connection);
        var visit = await VisitAsync(connection, patient, doctor);
        await RecordAsync(connection, patient, doctor, visit, "Draft", deleted: false);
        await RecordAsync(connection, patient, doctor, visit, "Draft", deleted: false);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());

        Assert.Equal(("P0001", $"Appointment {visit} has more than one live draft medical record; delete or sign all but one before this migration (Q-158)"),
            (refused.SqlState, refused.MessageText));
        // Nothing of this migration was applied: not in the history, no new column, both drafts as they were.
        Assert.Equal((Previous, 0L, 2L), (await LastMigrationAsync(connection), await PulseColumnsAsync(connection), await LiveDraftsAsync(connection)));
    }

    [Fact]
    [Trait("Risk", "R-122")]
    [Trait("Risk", "R-142")]
    [Trait("Scenario", "F-19.2")]
    [Trait("Scenario", "F-19.3")]
    public async Task Migration_OneLiveDraftPerVisit_IsApplied_AndExistingVersionsKeepTheirDoctor()
    {
        var (cs, db) = await PreviousDatabaseAsync();
        await using var owned = db;
        await using var connection = await OpenAsync(cs);
        var (patient, doctor) = await PatientAndDoctorAsync(connection);
        var visit = await VisitAsync(connection, patient, doctor);
        // One live draft of the visit, beside a deleted draft and a signed record of the same visit, which do not count.
        var live = await RecordAsync(connection, patient, doctor, visit, "Draft", deleted: false);
        await RecordAsync(connection, patient, doctor, visit, "Draft", deleted: true);
        await RecordAsync(connection, patient, doctor, visit, "Signed", deleted: false);
        await ExecuteAsync(connection, $"""
            INSERT INTO "MedicalRecordRevisions" ("MedicalRecordId", "Revision", "Diagnosis", "ChangedFields", "EditedByDoctorId", "EditedByUserName", "EditedAt")
            VALUES ({live}, 1, 'Migrated diagnosis', '', {doctor}, 'mig.doctor', now())
            """);

        await db.GetService<IMigrator>().MigrateAsync(ThisMigration); // only this migration: later ones are not what this test is about

        Assert.Equal((ThisMigration, 1L, 1L), (await LastMigrationAsync(connection), await PulseColumnsAsync(connection), await LiveDraftsAsync(connection)));
        await using var query = new NpgsqlCommand(
            """SELECT "EditedByDoctorId", "EditedByNurseId", "Diagnosis", "PulseBpm" FROM "MedicalRecordRevisions" """, connection);
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "the revision is still there");
        Assert.Equal(((int?)doctor, (int?)null, "Migrated diagnosis", (int?)null),
            (reader.IsDBNull(0) ? null : reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3)));
    }

    private async Task<(string, ApplicationDbContext)> PreviousDatabaseAsync()
    {
        var name = $"cmig_{Guid.NewGuid().ToString("N")[..8]}";
        await using (var connection = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync();
        }
        _databases.Add(name);
        var cs = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(cs).Options);
        await db.GetService<IMigrator>().MigrateAsync(Previous);
        return (cs, db);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string cs)
    {
        var connection = new NpgsqlConnection(cs);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<(int, int)> PatientAndDoctorAsync(NpgsqlConnection connection)
    {
        var service = await ScalarAsync(connection,
            """INSERT INTO "Services" ("Name", "Description") VALUES ('Migration service', '') RETURNING "Id" """);
        var patient = await ScalarAsync(connection, $"""
            INSERT INTO "Patients" ("FirstName", "LastName", "Email", "Phone", "DateOfBirth", "ServiceId")
            VALUES ('Test', 'Migrated', 'mig.patient@hospital.test', '+38761000000', '1980-01-01', {service}) RETURNING "Id"
            """);
        var doctor = await ScalarAsync(connection,
            """INSERT INTO "Doctors" ("FirstName", "LastName") VALUES ('Test', 'Doctor') RETURNING "Id" """);
        return (patient, doctor);
    }

    private static Task<int> VisitAsync(NpgsqlConnection connection, int patient, int doctor) => ScalarAsync(connection, $"""
        INSERT INTO "Appointments" ("PatientId", "DoctorId", "ScheduledAt", "DurationMinutes", "EndsAt", "Status", "CreatedAt")
        VALUES ({patient}, {doctor}, now() - interval '1 hour', 30, now() - interval '30 minutes', 'Completed', now()) RETURNING "Id"
        """);

    private static Task<int> RecordAsync(NpgsqlConnection connection, int patient, int doctor, int visit, string status, bool deleted) =>
        ScalarAsync(connection, $"""
            INSERT INTO "MedicalRecords" ("PatientId", "DoctorId", "AppointmentId", "Status", "CreatedAt", "DeletedAt", "SignedAt", "SignedByDoctorId")
            VALUES ({patient}, {doctor}, {visit}, '{status}', now(), {(deleted ? "now()" : "NULL")},
                    {(status == "Signed" ? "now()" : "NULL")}, {(status == "Signed" ? doctor.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")})
            RETURNING "Id"
            """);

    private static async Task<string> LastMigrationAsync(NpgsqlConnection connection)
    {
        await using var query = new NpgsqlCommand(
            """SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1""", connection);
        return (string)(await query.ExecuteScalarAsync())!;
    }

    private static async Task<long> PulseColumnsAsync(NpgsqlConnection connection)
    {
        await using var query = new NpgsqlCommand(
            """SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'MedicalRecords' AND column_name = 'PulseBpm'""", connection);
        return (long)(await query.ExecuteScalarAsync())!;
    }

    private static async Task<long> LiveDraftsAsync(NpgsqlConnection connection)
    {
        await using var query = new NpgsqlCommand(
            """SELECT COUNT(*) FROM "MedicalRecords" WHERE "Status" = 'Draft' AND "DeletedAt" IS NULL""", connection);
        return (long)(await query.ExecuteScalarAsync())!;
    }
}
