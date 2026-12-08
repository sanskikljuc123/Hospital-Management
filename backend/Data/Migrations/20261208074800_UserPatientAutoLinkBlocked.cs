using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class UserPatientAutoLinkBlocked : Migration
    {
        /// <summary>
        /// RISK_REGISTER Q-105: an account whose patient link an admin removed is not linked again at sign-in. Existing
        /// accounts start unblocked.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PatientAutoLinkBlocked",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PatientAutoLinkBlocked",
                table: "Users");
        }
    }
}
