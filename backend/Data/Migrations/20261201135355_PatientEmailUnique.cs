using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class PatientEmailUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // R-049 (RISK_REGISTER Q-053, Q-054, Q-056): one patient per email, required, stored trimmed and in lower
            // case. Patients without an email, or emails shared after trimming and lower-casing, stop the migration
            // with counts and patient ids only (ids are not personal data); nothing is changed, and a person cleans
            // the data by hand. The whole migration runs in one transaction, so a stop leaves the database as it was.
            // Trimmed characters: space, tab, carriage return, line feed (the API trims all white space before it
            // stores an email, so other characters cannot reach the table through it).
            migrationBuilder.Sql("""
                DO $$
                DECLARE
                    missing integer[];
                    shared text[];
                    parts text[] := '{}';
                BEGIN
                    SELECT array_agg("Id" ORDER BY "Id") INTO missing
                    FROM "Patients" WHERE "Email" IS NULL OR btrim("Email", ' ' || chr(9) || chr(13) || chr(10)) = '';

                    SELECT array_agg(ids ORDER BY first_id) INTO shared
                    FROM (SELECT string_agg("Id"::text, ', ' ORDER BY "Id") AS ids, min("Id") AS first_id
                          FROM "Patients"
                          WHERE "Email" IS NOT NULL AND btrim("Email", ' ' || chr(9) || chr(13) || chr(10)) <> ''
                          GROUP BY lower(btrim("Email", ' ' || chr(9) || chr(13) || chr(10)))
                          HAVING count(*) > 1) AS groups;

                    IF missing IS NOT NULL THEN
                        parts := parts || CASE WHEN cardinality(missing) = 1
                            THEN format('1 patient has no email (id %s)', missing[1])
                            ELSE format('%s patients have no email (ids %s)', cardinality(missing), array_to_string(missing, ', ')) END;
                    END IF;
                    IF shared IS NOT NULL THEN
                        parts := parts || CASE WHEN cardinality(shared) = 1
                            THEN format('1 email is shared by patients %s', shared[1])
                            ELSE format('%s emails are shared by patients %s', cardinality(shared), array_to_string(shared, '; ')) END;
                    END IF;
                    IF cardinality(parts) > 0 THEN
                        RAISE EXCEPTION 'Cannot make the patient email unique: %. Fix these records and restart.',
                            array_to_string(parts, ' and ');
                    END IF;

                    UPDATE "Patients" SET "Email" = lower(btrim("Email", ' ' || chr(9) || chr(13) || chr(10)))
                    WHERE "Email" <> lower(btrim("Email", ' ' || chr(9) || chr(13) || chr(10)));
                END $$;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Patients",
                type: "character varying(320)",
                maxLength: 320,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(320)",
                oldMaxLength: 320,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Patients_Email",
                table: "Patients",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Patients_Email",
                table: "Patients");

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Patients",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(320)",
                oldMaxLength: 320);
        }
    }
}
