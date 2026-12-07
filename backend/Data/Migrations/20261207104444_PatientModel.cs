using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class PatientModel : Migration
    {
        /// <summary>
        /// R-044 (RISK_REGISTER Q-094, Q-095, Q-016): first and last name, date of birth, the phone as E.164 text and the
        /// archive. Existing rows are converted, never dropped (R-086):
        /// <list type="bullet">
        /// <item>The stored name is trimmed and split at its first space: "Ana Maria Test" becomes "Ana" and "Maria Test";
        /// a name without a space becomes the last name with the first name "Unknown"; an empty or missing name becomes
        /// "Unknown Unknown". Each part is cut to 100 characters.</item>
        /// <item>Stored integer phones carry no country code, and putting "+" in front would invent one, so every phone
        /// becomes a fictional UK drama-range number from the patient id: "+447700900" and the last three digits of the
        /// id (id 7 becomes +447700900007). Phones are not unique, so repeats are allowed. The data is synthetic
        /// (Q-007).</item>
        /// <item>Every existing patient gets a synthetic date of birth between 1950 and 1999, from the id.</item>
        /// </list>
        /// Down is lossy: the name parts are joined with a space, and E.164 text does not fit an integer, so every phone
        /// becomes 0.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAt",
                table: "Patients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DateOfBirth",
                table: "Patients",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<string>(
                name: "FirstName",
                table: "Patients",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LastName",
                table: "Patients",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE "Patients" SET
                    "FirstName" = CASE
                        WHEN name = '' OR position(' ' in name) = 0 THEN 'Unknown'
                        ELSE left(split_part(name, ' ', 1), 100) END,
                    "LastName" = CASE
                        WHEN name = '' THEN 'Unknown'
                        WHEN position(' ' in name) = 0 THEN left(name, 100)
                        ELSE left(btrim(substr(name, position(' ' in name) + 1)), 100) END,
                    "DateOfBirth" = DATE '1950-01-01' + (("Id" * 37) % 18262)
                FROM (SELECT "Id" AS id, btrim(coalesce("UserName", '')) AS name FROM "Patients") AS source
                WHERE "Patients"."Id" = source.id;
                """);

            migrationBuilder.Sql(
                "ALTER TABLE \"Patients\" ALTER COLUMN \"Phone\" TYPE character varying(16) " +
                "USING '+447700900' || lpad((\"Id\" % 1000)::text, 3, '0');");

            migrationBuilder.DropColumn(
                name: "UserName",
                table: "Patients");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Patients_Phone",
                table: "Patients",
                sql: "\"Phone\" ~ '^\\+[1-9][0-9]{7,14}$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Patients_Phone",
                table: "Patients");

            migrationBuilder.AddColumn<string>(
                name: "UserName",
                table: "Patients",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("UPDATE \"Patients\" SET \"UserName\" = \"FirstName\" || ' ' || \"LastName\";");

            migrationBuilder.Sql("ALTER TABLE \"Patients\" ALTER COLUMN \"Phone\" TYPE integer USING 0;");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "Patients");

            migrationBuilder.DropColumn(
                name: "DateOfBirth",
                table: "Patients");

            migrationBuilder.DropColumn(
                name: "FirstName",
                table: "Patients");

            migrationBuilder.DropColumn(
                name: "LastName",
                table: "Patients");
        }
    }
}
