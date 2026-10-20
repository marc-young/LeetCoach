using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeetCoach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProblemExpectedMinutes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExpectedMinutes",
                table: "Problems",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Problems already stored get their Difficulty's default (Problem.DefaultExpectedMinutes).
            migrationBuilder.Sql(
                """
                UPDATE "Problems" SET "ExpectedMinutes" =
                    CASE "Difficulty" WHEN 'Easy' THEN 15 WHEN 'Medium' THEN 25 ELSE 40 END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExpectedMinutes",
                table: "Problems");
        }
    }
}
