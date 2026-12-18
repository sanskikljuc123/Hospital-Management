using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddendaAndCorrectionRequests : Migration
    {
        /// <summary>
        /// Phase D of the medical-records plan (RISK_REGISTER Q-163 … Q-169): addenda on signed records, with exactly one
        /// author, a doctor or a nurse; patients' correction requests, at most one open per record, an accepted one always
        /// with its addendum, a refused one always with its reason. New tables only; no existing row changes.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MedicalRecordAddenda",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MedicalRecordId = table.Column<int>(type: "integer", nullable: false),
                    Field = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    AuthorDoctorId = table.Column<int>(type: "integer", nullable: true),
                    AuthorNurseId = table.Column<int>(type: "integer", nullable: true),
                    AuthorUserName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MedicalRecordAddenda", x => x.Id);
                    table.CheckConstraint("CK_MedicalRecordAddenda_OneAuthor", "(\"AuthorDoctorId\" IS NULL) <> (\"AuthorNurseId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_MedicalRecordAddenda_Doctors_AuthorDoctorId",
                        column: x => x.AuthorDoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MedicalRecordAddenda_MedicalRecords_MedicalRecordId",
                        column: x => x.MedicalRecordId,
                        principalTable: "MedicalRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MedicalRecordAddenda_Nurses_AuthorNurseId",
                        column: x => x.AuthorNurseId,
                        principalTable: "Nurses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CorrectionRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MedicalRecordId = table.Column<int>(type: "integer", nullable: false),
                    PatientId = table.Column<int>(type: "integer", nullable: false),
                    Text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedByDoctorId = table.Column<int>(type: "integer", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RefusalReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AddendumId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorrectionRequests", x => x.Id);
                    table.CheckConstraint("CK_CorrectionRequests_AcceptedHasAddendum", "(\"Status\" = 'Accepted') = (\"AddendumId\" IS NOT NULL)");
                    table.CheckConstraint("CK_CorrectionRequests_DecidedByDoctor", "(\"Status\" IN ('Accepted', 'Refused')) = (\"DecidedByDoctorId\" IS NOT NULL)");
                    table.CheckConstraint("CK_CorrectionRequests_RefusedHasReason", "(\"Status\" = 'Refused') = (\"RefusalReason\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_CorrectionRequests_Doctors_DecidedByDoctorId",
                        column: x => x.DecidedByDoctorId,
                        principalTable: "Doctors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CorrectionRequests_MedicalRecordAddenda_AddendumId",
                        column: x => x.AddendumId,
                        principalTable: "MedicalRecordAddenda",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CorrectionRequests_MedicalRecords_MedicalRecordId",
                        column: x => x.MedicalRecordId,
                        principalTable: "MedicalRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CorrectionRequests_Patients_PatientId",
                        column: x => x.PatientId,
                        principalTable: "Patients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CorrectionRequests_AddendumId",
                table: "CorrectionRequests",
                column: "AddendumId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CorrectionRequests_DecidedByDoctorId",
                table: "CorrectionRequests",
                column: "DecidedByDoctorId");

            migrationBuilder.CreateIndex(
                name: "IX_CorrectionRequests_MedicalRecordId_Open",
                table: "CorrectionRequests",
                column: "MedicalRecordId",
                unique: true,
                filter: "\"Status\" = 'Open'");

            migrationBuilder.CreateIndex(
                name: "IX_CorrectionRequests_PatientId",
                table: "CorrectionRequests",
                column: "PatientId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecordAddenda_AuthorDoctorId",
                table: "MedicalRecordAddenda",
                column: "AuthorDoctorId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecordAddenda_AuthorNurseId",
                table: "MedicalRecordAddenda",
                column: "AuthorNurseId");

            migrationBuilder.CreateIndex(
                name: "IX_MedicalRecordAddenda_MedicalRecordId",
                table: "MedicalRecordAddenda",
                column: "MedicalRecordId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CorrectionRequests");

            migrationBuilder.DropTable(
                name: "MedicalRecordAddenda");
        }
    }
}
