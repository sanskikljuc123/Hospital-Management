using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class NurseEmailAndAutoLink : Migration
    {
        /// <summary>
        /// RISK_REGISTER Q-143: a nurse profile carries the official email and the HR employee number, each unique; a
        /// nurse account is linked to it at sign-in by the email, and a nurse link an admin removed stays removed.
        /// Existing profiles keep NULL in both columns, which the unique indexes allow more than once.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "NurseAutoLinkBlocked",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "Nurses",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmployeeNumber",
                table: "Nurses",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Nurses_Email",
                table: "Nurses",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Nurses_EmployeeNumber",
                table: "Nurses",
                column: "EmployeeNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Nurses_Email",
                table: "Nurses");

            migrationBuilder.DropIndex(
                name: "IX_Nurses_EmployeeNumber",
                table: "Nurses");

            migrationBuilder.DropColumn(
                name: "NurseAutoLinkBlocked",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "Nurses");

            migrationBuilder.DropColumn(
                name: "EmployeeNumber",
                table: "Nurses");
        }
    }
}
