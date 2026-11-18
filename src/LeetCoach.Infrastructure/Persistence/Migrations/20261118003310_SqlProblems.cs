using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeetCoach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SqlProblems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AlternativeSolution",
                table: "Problems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlausibleMistakes",
                table: "Problems",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "Schema",
                table: "Problems",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AlternativeSolution",
                table: "Problems");

            migrationBuilder.DropColumn(
                name: "PlausibleMistakes",
                table: "Problems");

            migrationBuilder.DropColumn(
                name: "Schema",
                table: "Problems");
        }
    }
}
