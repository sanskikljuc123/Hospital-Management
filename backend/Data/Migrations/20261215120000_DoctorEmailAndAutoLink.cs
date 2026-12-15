using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class DoctorEmailAndAutoLink : Migration
    {
        /// <summary>
        /// RISK_REGISTER Q-147: a doctor profile carries the official email and the HR employee number, each unique; a
        /// doctor account is linked to it at sign-in by the email, and a doctor link an admin removed stays removed.
        /// A doctor linked to an account gets that account's email, trimmed and in lower case (Q-147 2), unless another
        /// linked doctor's account or a nurse has the same one: that doctor keeps NULL, as do unlinked doctors, until an
        /// administrator enters it. The unique indexes allow NULL more than once.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "DoctorAutoLinkBlocked",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "Doctors",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmployeeNumber",
                table: "Doctors",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.Sql(BackfillLinkedDoctorEmails);

            migrationBuilder.CreateIndex(
                name: "IX_Doctors_Email",
                table: "Doctors",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Doctors_EmployeeNumber",
                table: "Doctors",
                column: "EmployeeNumber",
                unique: true);
        }

        internal const string BackfillLinkedDoctorEmails = """
            UPDATE "Doctors" AS d
            SET "Email" = lower(btrim(u."Email"))
            FROM "Users" AS u
            WHERE d."UserId" = u."Id"
              AND btrim(coalesce(u."Email", '')) <> ''
              AND NOT EXISTS (SELECT 1 FROM "Nurses" AS n WHERE n."Email" = lower(btrim(u."Email")))
              AND NOT EXISTS (
                  SELECT 1 FROM "Doctors" AS other JOIN "Users" AS ou ON other."UserId" = ou."Id"
                  WHERE other."Id" <> d."Id" AND lower(btrim(ou."Email")) = lower(btrim(u."Email")));
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Doctors_Email",
                table: "Doctors");

            migrationBuilder.DropIndex(
                name: "IX_Doctors_EmployeeNumber",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "DoctorAutoLinkBlocked",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Doctors");

            migrationBuilder.DropColumn(
                name: "EmployeeNumber",
                table: "Doctors");
        }
    }
}
