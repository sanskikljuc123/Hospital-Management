using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class Admissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Admissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PatientId = table.Column<int>(type: "integer", nullable: false),
                    DepartmentId = table.Column<int>(type: "integer", nullable: false),
                    ResponsibleDoctorId = table.Column<int>(type: "integer", nullable: false),
                    Type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AdmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DischargedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AdmittedByDoctorId = table.Column<int>(type: "integer", nullable: true),
                    AdmittedByNurseId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Admissions", x => x.Id);
                    table.CheckConstraint("CK_Admissions_DischargeAfterAdmission", "\"DischargedAt\" IS NULL OR \"DischargedAt\" > \"AdmittedAt\"");
                    table.CheckConstraint("CK_Admissions_DischargedHasTime", "(\"Status\" = 'Discharged') = (\"DischargedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_Admissions_OneAdmitter", "(\"AdmittedByDoctorId\" IS NULL) <> (\"AdmittedByNurseId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_Admissions_Doctors_AdmittedByDoctorId",
                        column: x => x.AdmittedByDoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Admissions_Doctors_ResponsibleDoctorId",
                        column: x => x.ResponsibleDoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Admissions_Nurses_AdmittedByNurseId",
                        column: x => x.AdmittedByNurseId,
                        principalTable: "Nurses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Admissions_Patients_PatientId",
                        column: x => x.PatientId,
                        principalTable: "Patients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_AdmittedByDoctorId",
                table: "Admissions",
                column: "AdmittedByDoctorId");

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_AdmittedByNurseId",
                table: "Admissions",
                column: "AdmittedByNurseId");

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_DepartmentId",
                table: "Admissions",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_PatientId_AdmittedAt",
                table: "Admissions",
                columns: new[] { "PatientId", "AdmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_PatientId_Open",
                table: "Admissions",
                column: "PatientId",
                unique: true,
                filter: "\"Status\" = 'Admitted'");

            migrationBuilder.CreateIndex(
                name: "IX_Admissions_ResponsibleDoctorId",
                table: "Admissions",
                column: "ResponsibleDoctorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Admissions");
        }
    }
}
