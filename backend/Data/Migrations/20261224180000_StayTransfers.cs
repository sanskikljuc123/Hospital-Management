using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class StayTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AdmissionChanges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AdmissionId = table.Column<int>(type: "integer", nullable: false),
                    FromDepartmentId = table.Column<int>(type: "integer", nullable: false),
                    ToDepartmentId = table.Column<int>(type: "integer", nullable: false),
                    FromDoctorId = table.Column<int>(type: "integer", nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdmissionChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AdmissionChanges_Admissions_AdmissionId",
                        column: x => x.AdmissionId,
                        principalTable: "Admissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AdmissionChanges_Doctors_FromDoctorId",
                        column: x => x.FromDoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionChanges_AdmissionId",
                table: "AdmissionChanges",
                column: "AdmissionId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionChanges_FromDepartmentId",
                table: "AdmissionChanges",
                column: "FromDepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AdmissionChanges_FromDoctorId",
                table: "AdmissionChanges",
                column: "FromDoctorId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdmissionChanges");
        }
    }
}
