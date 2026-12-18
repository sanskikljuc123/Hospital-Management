using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class NurseDraftAndVitals : Migration
    {
        /// <summary>
        /// Phase C of the medical-records plan (RISK_REGISTER Q-158 … Q-162): optional vital signs on records and their
        /// revisions, a nurse as the editor of a revision or the latest editor (exactly one editor per revision; existing
        /// revisions keep their doctor), and at most one live draft per visit. A database that already holds two live drafts
        /// of one visit stops here with the visit's id, so nobody's clinical text is hidden or changed without a decision.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE visit integer;
                BEGIN
                    SELECT "AppointmentId" INTO visit FROM "MedicalRecords"
                    WHERE "Status" = 'Draft' AND "DeletedAt" IS NULL AND "AppointmentId" IS NOT NULL
                    GROUP BY "AppointmentId" HAVING COUNT(*) > 1 LIMIT 1;
                    IF visit IS NOT NULL THEN
                        RAISE EXCEPTION 'Appointment % has more than one live draft medical record; delete or sign all but one before this migration (Q-158)', visit;
                    END IF;
                END $$;
                """);

            migrationBuilder.AddColumn<int>(
                name: "DiastolicMmHg",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastEditedByNurseId",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PulseBpm",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SpO2Percent",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SystolicMmHg",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TemperatureC",
                table: "MedicalRecords",
                type: "numeric(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightKg",
                table: "MedicalRecords",
                type: "numeric(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "EditedByDoctorId",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "DiastolicMmHg",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EditedByNurseId",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PulseBpm",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SpO2Percent",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SystolicMmHg",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "TemperatureC",
                table: "MedicalRecordRevisions",
                type: "numeric(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightKg",
                table: "MedicalRecordRevisions",
                type: "numeric(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecords_AppointmentId_LiveDraft",
                table: "MedicalRecords",
                column: "AppointmentId",
                unique: true,
                filter: "\"Status\" = 'Draft' AND \"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecords_LastEditedByNurseId",
                table: "MedicalRecords",
                column: "LastEditedByNurseId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MedicalRecords_OneLastEditor",
                table: "MedicalRecords",
                sql: "\"LastEditedByDoctorId\" IS NULL OR \"LastEditedByNurseId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecordRevisions_EditedByNurseId",
                table: "MedicalRecordRevisions",
                column: "EditedByNurseId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MedicalRecordRevisions_OneEditor",
                table: "MedicalRecordRevisions",
                sql: "(\"EditedByDoctorId\" IS NULL) <> (\"EditedByNurseId\" IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecordRevisions_Nurses_EditedByNurseId",
                table: "MedicalRecordRevisions",
                column: "EditedByNurseId",
                principalTable: "Nurses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecords_Nurses_LastEditedByNurseId",
                table: "MedicalRecords",
                column: "LastEditedByNurseId",
                principalTable: "Nurses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecordRevisions_Nurses_EditedByNurseId",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecords_Nurses_LastEditedByNurseId",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecords_AppointmentId_LiveDraft",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecords_LastEditedByNurseId",
                table: "MedicalRecords");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MedicalRecords_OneLastEditor",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecordRevisions_EditedByNurseId",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MedicalRecordRevisions_OneEditor",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "DiastolicMmHg",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "LastEditedByNurseId",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "PulseBpm",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "SpO2Percent",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "SystolicMmHg",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "TemperatureC",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "WeightKg",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "DiastolicMmHg",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "EditedByNurseId",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "PulseBpm",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "SpO2Percent",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "SystolicMmHg",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "TemperatureC",
                table: "MedicalRecordRevisions");

            migrationBuilder.DropColumn(
                name: "WeightKg",
                table: "MedicalRecordRevisions");

            migrationBuilder.AlterColumn<int>(
                name: "EditedByDoctorId",
                table: "MedicalRecordRevisions",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }
    }
}
