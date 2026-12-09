using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class MedicalRecordSigning : Migration
    {
        /// <summary>
        /// RISK_REGISTER Q-131 … Q-136: a record is a draft until the doctor of its appointment signs it. Every existing
        /// record becomes signed by its author at its creation time. A draft may have no diagnosis yet. A record keeps
        /// the appointment it documents, so such an appointment can no longer be deleted (Q-134).
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecords_Appointments_AppointmentId",
                table: "MedicalRecords");

            migrationBuilder.AlterColumn<string>(
                name: "Diagnosis",
                table: "MedicalRecords",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AlterColumn<string>(
                name: "Diagnosis",
                table: "MedicalRecordRevisions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "MedicalRecords",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SignedAt",
                table: "MedicalRecords",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SignedByDoctorId",
                table: "MedicalRecords",
                type: "integer",
                nullable: true);

            // Existing rows start as signed; new rows always set the status themselves.
            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "MedicalRecords",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Signed");

            migrationBuilder.Sql(
                "UPDATE \"MedicalRecords\" SET \"SignedByDoctorId\" = \"DoctorId\", \"SignedAt\" = \"CreatedAt\";");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecords_SignedByDoctorId",
                table: "MedicalRecords",
                column: "SignedByDoctorId");

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecords_Appointments_AppointmentId",
                table: "MedicalRecords",
                column: "AppointmentId",
                principalTable: "Appointments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecords_Doctors_SignedByDoctorId",
                table: "MedicalRecords",
                column: "SignedByDoctorId",
                principalTable: "Doctors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecords_Appointments_AppointmentId",
                table: "MedicalRecords");

            migrationBuilder.DropForeignKey(
                name: "FK_MedicalRecords_Doctors_SignedByDoctorId",
                table: "MedicalRecords");

            migrationBuilder.DropIndex(
                name: "IX_MedicalRecords_SignedByDoctorId",
                table: "MedicalRecords");

            migrationBuilder.DropColumn(name: "DeletedAt", table: "MedicalRecords");
            migrationBuilder.DropColumn(name: "SignedAt", table: "MedicalRecords");
            migrationBuilder.DropColumn(name: "SignedByDoctorId", table: "MedicalRecords");
            migrationBuilder.DropColumn(name: "Status", table: "MedicalRecords");

            migrationBuilder.Sql("UPDATE \"MedicalRecords\" SET \"Diagnosis\" = '' WHERE \"Diagnosis\" IS NULL;");
            migrationBuilder.Sql("UPDATE \"MedicalRecordRevisions\" SET \"Diagnosis\" = '' WHERE \"Diagnosis\" IS NULL;");

            migrationBuilder.AlterColumn<string>(
                name: "Diagnosis",
                table: "MedicalRecords",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Diagnosis",
                table: "MedicalRecordRevisions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000,
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalRecords_Appointments_AppointmentId",
                table: "MedicalRecords",
                column: "AppointmentId",
                principalTable: "Appointments",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
