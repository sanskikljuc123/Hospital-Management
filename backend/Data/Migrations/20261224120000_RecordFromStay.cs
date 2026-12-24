using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class RecordFromStay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AdmissionId",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StayDepartmentId",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecords_AdmissionId",
                table: "MedicalRecords",
                column: "AdmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft",
                table: "MedicalRecords",
                columns: new[] { "AdmissionId", "DoctorId" },
                unique: true,
                filter: "\"Status\" = 'Draft' AND \"DeletedAt\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MedicalRecords_OneSource",
                table: "MedicalRecords",
                sql: "\"AppointmentId\" IS NULL OR \"AdmissionId\" IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_MedicalRecords_StayDepartment",
                table: "MedicalRecords",
                sql: "(\"AdmissionId\" IS NULL) = (\"StayDepartmentId\" IS NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecords_Admissions_AdmissionId",
                table: "MedicalRecords",
                column: "AdmissionId",
                principalTable: "Admissions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecords_Admissions_AdmissionId",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecords_AdmissionId",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft",
                table: "MedicalRecords");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MedicalRecords_OneSource",
                table: "MedicalRecords");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MedicalRecords_StayDepartment",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "AdmissionId",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(
                name: "StayDepartmentId",
                table: "MedicalRecords");
        }
    }
}
